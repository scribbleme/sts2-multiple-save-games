extends SceneTree
# Godot 4.5.1: --headless --script pack.gd -- <source> <output.pck> [artwork.pck]
func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() < 2 or args.size() > 3:
		quit(1)
		return
	if args.size() == 3:
		if args[2].simplify_path() == args[1].simplify_path() or not ProjectSettings.load_resource_pack(args[2]):
			push_error("Supply a readable artwork pack and a separate output file.")
			quit(1)
			return
	var pack := PCKPacker.new()
	if pack.pck_start(args[1]) != OK:
		quit(1)
		return
	var locales := args[0].path_join("localization")
	var languages := DirAccess.get_directories_at(locales)
	if languages.is_empty():
		push_error("No localization directories found at " + locales)
		quit(1)
		return
	for lang in languages:
		var path := "%s/main_menu_ui.json" % lang
		if pack.add_file("res://MultipleSaveGames/localization/" + path, locales.path_join(path)) != OK:
			quit(1)
			return
	for filename in ["ArchivBG.png", "Dialog.png", "MenuPaper.png", "MenuSymbol.png"]:
		var resource: String = "res://MultipleSaveGames/art/" + filename
		var source := args[0].path_join("assets/" + filename)
		if not FileAccess.file_exists(source) and args.size() == 3:
			source = resource
		if pack.add_file(resource, source) != OK:
			quit(1)
			return
	quit(0 if pack.flush() == OK else 1)
