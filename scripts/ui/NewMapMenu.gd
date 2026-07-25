extends CanvasLayer
## Modal "new map" menu: small/medium/large or cancel. Locks the camera while open.

@export var editor_path: NodePath

var _editor: Node
var _panel: Control
var _seed_label: Label


func _ready() -> void:
	_editor = get_node_or_null(editor_path)
	layer = 2
	_build_ui()
	hide_menu()


func _build_ui() -> void:
	# Dim background that blocks input to the map behind it.
	var bg := ColorRect.new()
	bg.color = Color(0, 0, 0, 0.6)
	bg.anchor_right = 1.0
	bg.anchor_bottom = 1.0
	bg.mouse_filter = Control.MOUSE_FILTER_STOP
	add_child(bg)
	_panel = bg

	var panel := PanelContainer.new()
	panel.anchor_left = 0.5
	panel.anchor_top = 0.5
	panel.anchor_right = 0.5
	panel.anchor_bottom = 0.5
	panel.offset_left = -100
	panel.offset_top = -145
	panel.offset_right = 100
	panel.offset_bottom = 145
	bg.add_child(panel)

	var vbox := VBoxContainer.new()
	vbox.add_theme_constant_override("separation", 8)
	panel.add_child(vbox)

	var title := Label.new()
	title.text = "New Map"
	title.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	vbox.add_child(title)

	# Generate a landscape, or start from a blank slab of sand.
	var gen := CheckBox.new()
	gen.text = "Generate map"
	gen.button_pressed = true
	gen.toggled.connect(func(pressed: bool):
		if _editor != null:
			_editor.SetGenerateMaps(pressed))
	vbox.add_child(gen)

	# Wrapping joins the east and west edges into a cylinder (a "planet").
	var wrap := CheckBox.new()
	wrap.text = "Wrapping"
	wrap.button_pressed = false
	wrap.toggled.connect(func(pressed: bool):
		if _editor != null:
			_editor.SetWrapping(pressed))
	vbox.add_child(wrap)

	# Dimensions must stay multiples of the 5x5 chunk size.
	_add_button(vbox, "Small (60x45)", func(): _create(60, 45))
	_add_button(vbox, "Medium (120x90)", func(): _create(120, 90))
	_add_button(vbox, "Large (240x180)", func(): _create(240, 180))
	_add_button(vbox, "Cancel", hide_menu)

	_seed_label = Label.new()
	_seed_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	_seed_label.add_theme_font_size_override("font_size", 11)
	vbox.add_child(_seed_label)


func _add_button(vbox: VBoxContainer, text: String, cb: Callable) -> void:
	var b := Button.new()
	b.text = text
	b.custom_minimum_size = Vector2(180, 30)
	b.pressed.connect(cb)
	vbox.add_child(b)


func _create(x: int, z: int) -> void:
	if _editor != null:
		_editor.CreateNewMap(x, z)
		# Surface the seed so a map worth keeping can be regenerated later.
		if _seed_label != null and _editor.has_method("GetMapSeed"):
			_seed_label.text = "seed: %d" % _editor.GetMapSeed()
	hide_menu()


func open_menu() -> void:
	_panel.show()
	_set_locked(true)


func hide_menu() -> void:
	_panel.hide()
	_set_locked(false)


func _set_locked(locked: bool) -> void:
	# Toggle camera processing via the C# static Locked property indirectly:
	# the editor exposes a helper that forwards to HexMapCamera.
	if _editor != null and _editor.has_method("SetCameraLocked"):
		_editor.SetCameraLocked(locked)
