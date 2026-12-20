using Godot;
using System.Globalization;

namespace MultipleSaveGames;

internal record PlayerView(string Name, Texture2D? Icon, string? Character);
internal enum Operation { Start, Resume, Rename, GiveUp }

internal sealed class Picker
{
    private readonly ArchiveScreen surface;
    private readonly Control canvas = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Func<Slot?, Naming> loadNames;
    private readonly List<Button> namingButtons = [];
    private Naming? automatic;
    private LineEdit? nameField;
    internal Control PreferredFocus => overlay.Visible ? (Control?)nameField ?? submit ?? create
        : selected != null && choices.TryGetValue(selected.File, out var choice) ? choice : create;
    private readonly Viewport viewport;
    private readonly Control page = new();
    private readonly Control overlay = new() { Visible = false };
    private readonly Control preview = new();
    private readonly VBoxContainer rows = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Dictionary<string, Button> choices = [];
    private readonly Dictionary<string, PlayerView[]> members = [];
    private readonly Func<string, string> tr;
    private readonly CultureInfo culture;
    private readonly Func<Slot[]> list;
    private readonly Func<Slot, PlayerView[]> resolve;
    private readonly Func<Operation, Slot?, string?, Task<bool>> execute;
    private readonly Action closed;
    private readonly Func<bool> saving;
    private Button? resume, submit;
    private readonly Action? openKeyboard, closeKeyboard;
    private bool keyboardRequested, startPrompt;
    private readonly Button back, create;
    private readonly Button? import;
    private readonly Func<(int Imported, int Conflicts)>? copyRuns;
    private Button? giveUp, rename;
    private readonly Label status;
    private Slot? selected;
    private Control? returnFocus;
    private bool busy, finished;

    internal Picker(ArchiveScreen parent, Font font, Func<string, string> tr, CultureInfo culture, Func<Slot[]> list,
        Func<Slot, PlayerView[]> resolve, Func<Operation, Slot?, string?, Task<bool>> execute, Action closed, Action chooseMode, Func<Slot?, Naming> loadNames, Func<bool>? saving = null,
        Action? openKeyboard = null, Action? closeKeyboard = null, Func<(int Imported, int Conflicts)>? copyRuns = null)
    {
        this.tr = tr; this.culture = culture; this.list = list; this.resolve = resolve; this.execute = execute; this.closed = closed;
        this.copyRuns = copyRuns;
        this.loadNames = loadNames;
        this.saving = saving ?? (() => false);
        this.openKeyboard = openKeyboard; this.closeKeyboard = closeKeyboard;
        surface = parent;
        viewport = parent.GetViewport();
        surface.Theme = new Theme { DefaultFont = font, DefaultFontSize = 20 };
        var background = Ui.ArtRect(Ui.Texture("ArchivBG"));
        background.Name = "ArchiveBackground";
        background.StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered;
        background.ClipContents = true;
        surface.AddChild(background);
        background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        surface.AddChild(canvas);
        canvas.Size = new Vector2(1280, 720);
        canvas.AddChild(page);
        page.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Ui.Box(page, Ui.Label(tr("list"), 48, Ui.Cream), 75, 31, 978, 69);
        var scroll = Ui.Box(page, new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true, Name = "SaveList" }, 77, 147, 625, 443);
        var bar = scroll.GetVScrollBar();
        bar.CustomMinimumSize = new Vector2(7, 0);
        bar.AddThemeStyleboxOverride("scroll", Ui.ScrollStyle("293632"));
        bar.AddThemeStyleboxOverride("grabber", Ui.ScrollStyle("b1ad96"));
        bar.AddThemeStyleboxOverride("grabber_highlight", Ui.ScrollStyle("decfa0"));
        bar.AddThemeStyleboxOverride("grabber_pressed", Ui.ScrollStyle("e8d8b5"));
        rows.AddThemeConstantOverride("separation", 5);
        scroll.AddChild(rows);
        Ui.Box(page, preview, 744, 133, 475, 461);
        back = Ui.Box(page, Ui.Button(tr("back"), Close), 77, 621, 162, 49);
        void ChooseMode()
        {
            try { chooseMode(); }
            catch (Exception error) { GD.PushWarning(error.Message); Fail("startError"); }
        }
        create = Ui.Box(page, Ui.Button(tr("new"), ChooseMode, true), 502, 621, 200, 49);
        if (copyRuns != null)
            import = Ui.Box(page, Ui.Button(tr("import"), ImportDialog, true), 1018, 621, 200, 49);
        status = Ui.Box(page, Ui.Label("", 18, Ui.Gold), 738, 598, copyRuns == null ? 480 : 268, 100);
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        canvas.AddChild(overlay);
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        surface.Resized += Resize;
        Resize();
        var timer = new Godot.Timer { WaitTime = .2, Autostart = true };
        timer.Timeout += UpdateAvailability;
        surface.AddChild(timer);
    }

    internal void HandleInput(InputEvent input)
    {
        if (finished || busy || !surface.IsVisibleInTree()) return;
        if (input.IsAction("ui_cancel") || input is InputEventKey { Keycode: Key.Escape }
            || input is InputEventJoypadButton { ButtonIndex: JoyButton.B } && !input.IsAction("ui_select"))
        {
            viewport.SetInputAsHandled();
            if (!input.IsPressed()) Back();
            return;
        }
        if (input is not (InputEventJoypadButton or InputEventAction)) return;
        if (openKeyboard != null && viewport.GuiGetFocusOwner() is LineEdit &&
            (input.IsAction("ui_select") || input.IsAction("ui_accept") || input is InputEventJoypadButton { ButtonIndex: JoyButton.A }))
        {
            viewport.SetInputAsHandled();
            if (input.IsPressed()) { keyboardRequested = true; openKeyboard(); }
            return;
        }
        // STS2 uses ui_select for rebinding; Godot BaseButton uses ui_accept.
        string? action = input.IsAction("ui_select") ? "ui_accept" : input is InputEventJoypadButton pad
            ? pad.ButtonIndex switch
            {
                JoyButton.A => "ui_accept", JoyButton.DpadUp => "ui_up", JoyButton.DpadDown => "ui_down",
                JoyButton.DpadLeft => "ui_left", JoyButton.DpadRight => "ui_right", _ => null
            } : null;
        if (action == null || input.IsAction(action)) return;
        viewport.SetInputAsHandled();
        viewport.PushInput(new InputEventAction { Action = action, Pressed = input.IsPressed() });
    }

    internal void ShowStartPrompt()
    {
        startPrompt = true;
        var names = loadNames(null);
        if (names.Mode == "automatic" && names.Pick() is { } name)
        {
            automatic = names;
            page.Hide();
            Run(Operation.Start, name);
        }
        else NameDialog(false, names);
    }

    internal void Show()
    {
        Resize();
        Reload(null);
    }

    private void Resize()
    {
        var size = surface.Size;
        float scale = Math.Min(size.X / canvas.Size.X, size.Y / canvas.Size.Y);
        canvas.Scale = Vector2.One * scale;
        canvas.Position = (size - canvas.Size * scale) / 2;
    }

    private void UpdateAvailability()
    {
        if (finished || !surface.IsVisibleInTree()) return;
        bool disabled = saving() || busy;
        foreach (var button in namingButtons) button.Disabled = disabled;
        back.Disabled = busy;
        create.Disabled = disabled;
        if (import != null) import.Disabled = disabled;
        if (resume != null) resume.Disabled = disabled;
        if (rename != null) rename.Disabled = disabled;
        if (giveUp != null) giveUp.Disabled = disabled;
        if (submit != null) submit.Disabled = disabled;
    }

    private string Title(Slot slot) => slot.Name ?? tr("original");
    private string Saved(Preview? p) => p?.Saved?.ToLocalTime().ToString("g", culture) ?? "";
    private string Progress(Preview? p) => Join(
        p?.Act is int a ? $"{tr("act")} {a}" : "", p?.Floor is int f ? $"{tr("floor")} {f}" : "");
    private static string Join(params string[] parts) => string.Join("  ·  ", parts.Where(s => s.Length > 0));

    private void Reload(string? preferred)
    {
        choices.Clear(); members.Clear(); Ui.Clear(rows);
        Slot[] slots;
        try { slots = list(); }
        catch (Exception e) { GD.PushWarning(e.Message); Fail("listError"); selected = null; Details(); create.GrabFocus(); return; }
        foreach (var slot in slots)
        {
            var players = members[slot.File] = resolve(slot);
            var row = Ui.ListButton(() => Select(slot));
            row.Name = "Slot" + choices.Count;
            rows.AddChild(row);
            var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            row.AddChild(line);
            line.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            line.OffsetLeft = 22; line.OffsetRight = -18;
            line.AddThemeConstantOverride("separation", 10);
            var text = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore,
                Alignment = BoxContainer.AlignmentMode.Center, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            text.AddThemeConstantOverride("separation", 0);
            line.AddChild(text);
            text.AddChild(Ui.Label(Title(slot), 24, Ui.Cream));
            var details = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            details.AddThemeConstantOverride("separation", 5);
            text.AddChild(details);
            string progress = Progress(slot.Data);
            if (progress.Length > 0)
            {
                if (players.Any(p => p.Icon != null)) progress += "  ·";
                var progressLabel = Ui.Label(progress, 18, Ui.Cream);
                progressLabel.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
                details.AddChild(progressLabel);
            }
            foreach (var player in players)
            {
                if (player.Icon == null) continue;
                var icon = Ui.ArtRect(player.Icon);
                icon.CustomMinimumSize = new Vector2(20, 20);
                details.AddChild(icon);
            }
            if (slot.Data?.Saved?.ToLocalTime() is DateTimeOffset stamp)
            {
                string format = culture.TwoLetterISOLanguageName == "de" ? "dd.MM. HH:mm" : "MMM d HH:mm";
                var date = Ui.Label(stamp.ToString(format, culture), 18, Ui.Muted);
                date.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
                line.AddChild(date);
            }
            row.AccessibilityName = string.Join(", ", new[] { Title(slot), string.Join(", ", players.Select(p => p.Name)), Saved(slot.Data) }.Where(t => t.Length > 0));
            choices.Add(slot.File, row);
        }
        selected = slots.FirstOrDefault(s => s.File == preferred) ?? slots.FirstOrDefault();
        if (selected is null)
        {
            var empty = Ui.Label(tr("empty"), 22, Ui.Cream);
            empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            rows.AddChild(empty); Details(); create.GrabFocus();
        }
        else { Select(selected); choices[selected.File].GrabFocus(); }
    }

    private void Select(Slot slot)
    {
        selected = slot;
        status.Text = "";
        foreach (var (key, row) in choices)
        {
            bool active = key == slot.File;
            row.AddThemeStyleboxOverride("normal", Ui.RowStyle(active, false));
            row.AddThemeStyleboxOverride("hover", Ui.RowStyle(active, true));
        }
        Details();
    }

    private void Details()
    {
        Ui.Clear(preview); resume = null; giveUp = null; rename = null;
        if (selected is not { } slot) return;
        var title = Ui.Box(preview, Ui.Label(Title(slot), 34, Ui.Cream), 0, 0, 465, 54);
        title.TooltipText = Title(slot);
        title.MouseFilter = Control.MouseFilterEnum.Pass;
        var p = slot.Data;
        string mode = p?.Mode?.ToLowerInvariant() switch
        {
            "standard" => tr("standard"), "custom" => tr("custom"), "daily" => tr("daily"),
            "blitz" => tr("native.BLITZ.title"), "dread" => tr("native.DREAD.title"), _ => ""
        };
        if (p?.IsCustom == true)
            mode = mode.Length == 0 || p.Mode?.ToLowerInvariant() is "standard" or "custom"
                ? tr("custom") : Join(tr("custom"), mode);
        Ui.Box(preview, Ui.Label(Join(mode, p?.Ascension is int a ? $"{tr("ascension")} {a}" : ""), 20, Ui.Gold), 0, 52, 462, 34);
        Ui.Box(preview, Ui.Label(Progress(p), 21, Ui.Cream), 0, 91, 462, 34);
        var players = members[slot.File];
        if (players.Length > 0)
        {
            Ui.Box(preview, Ui.Label(tr("players"), 17, Ui.Muted), 0, 133, 453, 27);
            var scroll = Ui.Box(preview, new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }, 0, 160, 452, 135);
            var group = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            group.AddThemeConstantOverride("separation", 1); scroll.AddChild(group);
            foreach (var player in players)
            {
                var line = new HBoxContainer(); group.AddChild(line);
                line.AddThemeConstantOverride("separation", 10);
                if (player.Icon != null)
                {
                    var icon = Ui.ArtRect(player.Icon); icon.CustomMinimumSize = new Vector2(31, 31); line.AddChild(icon);
                }
                var label = Ui.Label(player.Name, 19, Ui.Cream); label.TooltipText = Join(player.Name, player.Character ?? "");
                label.MouseFilter = Control.MouseFilterEnum.Pass;
                label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                line.AddChild(label);
            }
        }
        if (Saved(p) is { Length: > 0 } stamp)
            Ui.Box(preview, Ui.Label($"{tr("lastSaved")}  {stamp}", 18, Ui.Muted), 0, 298, 465, 31);
        resume = Ui.Box(preview, Ui.Button(tr("resume"), () => Run(Operation.Resume), true), 0, 343, 169, 51);
        rename = Ui.Box(preview, Ui.Button(tr("rename"), () => NameDialog(true), true), 180, 343, 155, 51);
        giveUp = Ui.Box(preview, Ui.Button(tr("giveUp"), () => Run(Operation.GiveUp)), 346, 343, 131, 51);
        UpdateAvailability();
    }

    private void ImportDialog()
    {
        if (busy || saving() || copyRuns == null) return;
        returnFocus = import;
        page.Hide(); overlay.Show(); Ui.Clear(overlay);
        Ui.Box(overlay, Ui.ArtRect(Ui.Texture("Dialog")), 76, 103, 1128, 418);
        Ui.Box(overlay, Ui.Label(tr("import"), 32, Ui.Cream), 170, 164, 938, 54);
        var body = Ui.Box(overlay, Ui.Label(tr("importBody"), 22, Ui.Cream), 172, 213, 930, 94);
        body.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var note = Ui.Box(overlay, Ui.Label(tr("importNote"), 18, Ui.Gold), 172, 304, 930, 52);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var cancel = Ui.Box(overlay, Ui.Button(tr("back"), CancelDialog), 172, 365, 202, 50);
        void Confirm()
        {
            if (busy || saving()) return;
            busy = true;
            try
            {
                var (count, conflicts) = copyRuns();
                busy = false;
                CancelDialog();
                Reload(null);
                status.Text = conflicts == 0 ? tr("importResult").Replace("{count}", count.ToString(culture)) :
                    tr("importConflicts").Replace("{count}", count.ToString(culture)).Replace("{skipped}", conflicts.ToString(culture));
            }
            catch (Exception error)
            {
                GD.PushWarning(error.Message);
                body.Text = tr("importError");
            }
            finally { busy = false; UpdateAvailability(); }
        }
        submit = Ui.Box(overlay, Ui.Button(tr("import"), Confirm, true), 908, 365, 202, 50);
        cancel.FocusNeighborRight = cancel.GetPathTo(submit);
        submit.FocusNeighborLeft = submit.GetPathTo(cancel);
        cancel.GrabFocus();
    }

    private void NameDialog(bool editing, Naming? snapshot = null, string? retry = null, string? failure = null)
    {
        if (finished || busy && retry == null || editing && selected == null) return;
        var names = snapshot ?? loadNames(selected);
        bool setup = !editing && names.Mode == null;
        string mode = names.Mode ?? "manual";
        returnFocus = editing ? rename : create;
        page.Hide(); overlay.Show(); Ui.Clear(overlay);
        namingButtons.Clear();
        int offset = setup ? 180 : 0;
        var texture = Ui.Texture("Dialog");
        if (setup)
        {
            // Keep the original horizontal scale and protect both notches and transparent gutters.
            float scale = 1128f / texture.GetWidth();
            Ui.Box(overlay, new NinePatchRect
            {
                Texture = texture, PatchMarginTop = 165, PatchMarginBottom = 165,
                PatchMarginLeft = 225, PatchMarginRight = 225, Scale = Vector2.One * scale,
                MouseFilter = Control.MouseFilterEnum.Ignore
            }, 76, 0, texture.GetWidth(), 720 / scale);
        }
        else Ui.Box(overlay, Ui.ArtRect(texture), 76, 103, 1128, 418);
        Ui.Box(overlay, Ui.Label(tr(editing ? "renameTitle" : "new"), 32, Ui.Cream), 170, setup ? 98 : 190, 938, 48);
        Ui.Box(overlay, Ui.Label(tr("name"), 19, Ui.Muted), 172, 236 + offset, 934, 29);
        string initial = editing ? Title(selected!) : retry ?? (mode == "suggested" ? names.Pick() ?? "" : "");
        var field = Ui.Box(overlay, new LineEdit { MaxLength = Math.Max(RunFiles.MaxNameLength, initial.Length), Text = initial }, 172, 269 + offset, 872, 51);
        nameField = field;
        field.AddThemeFontSizeOverride("font_size", 22);
        field.AddThemeStyleboxOverride("normal", Ui.Style("17272c", "657471"));
        field.AddThemeStyleboxOverride("focus", Ui.Style("17272c", "ffe466"));
        var error = Ui.Box(overlay, Ui.Label(failure ?? "", 18, Ui.Gold), 172, 322 + offset, 938, 30);
        void Change(string? choice)
        {
            if (busy || finished || saving() || choice == mode) return;
            if (choice != null) mode = choice;
            field.Text = choice == "manual" ? "" : names.Pick(field.Text) ?? field.Text;
            field.CaretColumn = field.Text.Length;
            error.Text = "";
        }
        if (setup)
        {
            var question = Ui.Box(overlay, Ui.Label(tr("naming"), 21, Ui.Gold), 172, 140, 938, 55);
            question.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            var group = new ButtonGroup();
            int y = 201;
            foreach (string key in new[] { "manual", "suggested", "automatic" })
            {
                var option = Ui.Box(overlay, Ui.Radio(tr(key), tr(key + "Hint"), group, key == mode, () => Change(key)),
                    172, y, 938, 68);
                if (namingButtons.LastOrDefault() is { } previous)
                {
                    previous.FocusNeighborBottom = previous.GetPathTo(option);
                    option.FocusNeighborTop = option.GetPathTo(previous);
                }
                namingButtons.Add(option);
                y += 70;
            }
            field.FocusNeighborTop = field.GetPathTo(namingButtons[^1]);
            namingButtons[^1].FocusNeighborBottom = namingButtons[^1].GetPathTo(field);
            foreach (var option in namingButtons) option.FocusNeighborRight = option.GetPathTo(field);
        }
        var roll = Ui.Box(overlay, Ui.DiceButton(tr("randomHint"), () => Change(null)), 1056, 269 + offset, 54, 51);
        roll.Disabled = names.Names.Length == 0;
        if (!roll.Disabled) namingButtons.Add(roll);
        if (!roll.Disabled)
        {
            field.FocusNeighborRight = field.GetPathTo(roll);
            roll.FocusNeighborLeft = roll.GetPathTo(field);
        }
        void Submit()
        {
            if (busy || finished || saving()) return;
            if (editing && field.Text == initial) { CancelDialog(); return; }
            string name;
            try { name = RunFiles.Validate(field.Text); }
            catch (ArgumentException e) { error.Text = tr(e.Message); field.GrabFocus(); return; }
            if (setup) names.Confirm(mode);
            Run(editing ? Operation.Rename : Operation.Start, name, error);
        }
        Ui.Box(overlay, Ui.Button(tr("cancel"), CancelDialog), 172, 365 + offset, 181, 50);
        submit = Ui.Box(overlay, Ui.Button(tr(editing ? "save" : "start"), Submit, true), 929, 365 + offset, 181, 50);
        field.TextSubmitted += _ => submit?.GrabFocus();
        field.TextChanged += _ => error.Text = "";
        if (field.IsVisibleInTree()) field.GrabFocus(); if (editing) field.SelectAll();
    }

    private void DismissKeyboard()
    {
        if (!keyboardRequested) return;
        keyboardRequested = false;
        closeKeyboard?.Invoke();
    }

    private void CancelDialog()
    {
        if (busy) return;
        if (startPrompt) { Close(); return; }
        DismissKeyboard(); namingButtons.Clear(); nameField = null; submit = null; overlay.Hide(); Ui.Clear(overlay); page.Show();
        if (returnFocus is { } trigger) surface.RestoreFocus(trigger);
    }

    private async void Run(Operation operation, string? name = null, Label? fieldError = null)
    {
        if (busy || finished) return;
        DismissKeyboard();
        busy = true;
        var slot = selected;
        UpdateAvailability();
        try
        {
            bool leave = await execute(operation, slot, name);
            if (leave) { Close(); return; }
            if (!GodotObject.IsInstanceValid(surface) || !surface.IsVisibleInTree()) return;
            namingButtons.Clear(); nameField = null; submit = null; overlay.Hide(); page.Show(); Ui.Clear(overlay);
            Reload(slot?.File);
        }
        catch (Exception e)
        {
            if (!GodotObject.IsInstanceValid(surface) || !surface.IsVisibleInTree()) return;
            GD.PushWarning(e.GetBaseException().Message);
            string key = e is SaveBusyException ? "saving" : operation switch
            { Operation.Start => "startError", Operation.Resume => "loadError", Operation.GiveUp => "giveUpError", _ => "renameError" };
            if (automatic is { } snapshot && operation == Operation.Start)
            {
                automatic = null;
                NameDialog(false, snapshot, name, tr(key));
            }
            else if (fieldError != null) { fieldError.Text = tr(key); nameField?.GrabFocus(); }
            else { Fail(key); PreferredFocus.GrabFocus(); }
        }
        finally { busy = false; if (!finished && GodotObject.IsInstanceValid(surface)) UpdateAvailability(); }
    }

    private void Fail(string key) => status.Text = tr(key);

    private void Back()
    {
        if (busy) return;
        if (overlay.Visible) CancelDialog();
        else Close();
    }

    private void Close()
    {
        if (finished) return;
        finished = true;
        DismissKeyboard();
        closed();
    }
}

internal sealed class SaveBusyException : InvalidOperationException;
