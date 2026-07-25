extends PanelContainer
## Map editor UI. A compact, scrollable, grouped panel that drives the C#
## HexMapEditor. UI glue lives in GDScript by design.
##
## Layout: fixed header (mode + terrain), then a scrollable body of collapsible
## sections, then a fixed footer (map file actions). This keeps everything
## reachable regardless of window height.

@export var editor_path: NodePath
@export var game_ui_path: NodePath
@export var new_map_menu_path: NodePath
@export var save_load_menu_path: NodePath
@export var colors: PackedColorArray = PackedColorArray([
	Color(0.85, 0.78, 0.5), Color(0.32, 0.6, 0.3), Color(0.4, 0.55, 0.85),
	Color(0.5, 0.38, 0.26), Color(0.9, 0.92, 0.96),
])

const PANEL_WIDTH := 190

var _editor: Node
var _game_ui: Node
var _new_map_menu: Node
var _save_load_menu: Node


func _ready() -> void:
	_editor = get_node_or_null(editor_path)
	_game_ui = get_node_or_null(game_ui_path)
	_new_map_menu = get_node_or_null(new_map_menu_path)
	_save_load_menu = get_node_or_null(save_load_menu_path)

	# Anchor to the top-left and cap the height so the body can scroll.
	anchor_left = 0.0
	anchor_top = 0.0
	offset_left = 8
	offset_top = 8
	offset_bottom = 8
	anchor_bottom = 1.0
	custom_minimum_size = Vector2(PANEL_WIDTH + 20, 0)

	var root := VBoxContainer.new()
	root.add_theme_constant_override("separation", 6)
	add_child(root)

	# --- Fixed header: edit mode + terrain (the two things used most). --------
	var edit_mode := CheckButton.new()
	edit_mode.text = "Edit mode"
	edit_mode.tooltip_text = "On: paint cells. Off: click to find paths."
	edit_mode.button_pressed = true
	edit_mode.toggled.connect(func(t):
		_call_editor(t, "SetEditMode")
		if _game_ui != null:
			_game_ui.call("SetEditMode", t))
	root.add_child(edit_mode)
	# Reflect the default into the editor immediately.
	_call_editor(true, "SetEditMode")
	if _game_ui != null:
		_game_ui.call("SetEditMode", true)

	root.add_child(_header("Terrain"))
	root.add_child(_terrain_row())

	root.add_child(_hsep())

	# --- Scrollable body of collapsible sections. -----------------------------
	var scroll := ScrollContainer.new()
	scroll.size_flags_vertical = Control.SIZE_EXPAND_FILL
	scroll.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	root.add_child(scroll)

	var body := VBoxContainer.new()
	body.add_theme_constant_override("separation", 4)
	body.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	scroll.add_child(body)

	# Elevation & water.
	var terrain_sec := _section(body, "Elevation & Water", true)
	_slider_row(terrain_sec, "Elevation", 0, 6, true, "SetApplyElevation", "SetElevation")
	_slider_row(terrain_sec, "Water", 0, 6, true, "SetApplyWaterLevel", "SetWaterLevel")

	# Brush (always visible, own tiny section).
	var brush_sec := _section(body, "Brush", true)
	_slider_row(brush_sec, "Size", 0, 4, false, "", "SetBrushSize")

	# Features.
	var feat_sec := _section(body, "Features", false)
	_slider_row(feat_sec, "Urban", 0, 3, true, "SetApplyUrbanLevel", "SetUrbanLevel")
	_slider_row(feat_sec, "Farm", 0, 3, true, "SetApplyFarmLevel", "SetFarmLevel")
	_slider_row(feat_sec, "Plant", 0, 3, true, "SetApplyPlantLevel", "SetPlantLevel")
	_slider_row(feat_sec, "Special", 0, 3, true, "SetApplySpecialIndex", "SetSpecialIndex")

	# Rivers / Roads / Walls tri-state modes.
	var edge_sec := _section(body, "Rivers / Roads / Walls", false)
	_mode_row(edge_sec, "River", "SetRiverMode")
	_mode_row(edge_sec, "Road", "SetRoadMode")
	_mode_row(edge_sec, "Walls", "SetWalledMode")

	# View toggles.
	var view_sec := _section(body, "View", false)
	_check(view_sec, "Show grid", false, "ShowGrid")
	_check(view_sec, "Show labels", false, "ShowUI")
	_check(view_sec, "Show map data", false, "ShowMapData")

	root.add_child(_hsep())

	# --- Fixed footer: map file actions. --------------------------------------
	var new_btn := Button.new()
	new_btn.text = "New Map"
	new_btn.pressed.connect(_on_new_map)
	root.add_child(new_btn)

	var file_row := HBoxContainer.new()
	file_row.add_theme_constant_override("separation", 4)
	root.add_child(file_row)
	file_row.add_child(_footer_button("Save", _on_save))
	file_row.add_child(_footer_button("Load", _on_load))


# --- Section builders -------------------------------------------------------

## A collapsible group. Returns the content VBox to add rows to.
func _section(parent: VBoxContainer, title: String, open: bool) -> VBoxContainer:
	var content := VBoxContainer.new()
	content.add_theme_constant_override("separation", 3)
	content.visible = open

	var toggle := Button.new()
	toggle.toggle_mode = true
	toggle.button_pressed = open
	toggle.alignment = HORIZONTAL_ALIGNMENT_LEFT
	toggle.text = _section_title(title, open)
	toggle.toggled.connect(func(pressed: bool):
		content.visible = pressed
		toggle.text = _section_title(title, pressed))
	parent.add_child(toggle)
	parent.add_child(content)
	return content


func _section_title(title: String, open: bool) -> String:
	return ("▼ " if open else "▶ ") + title


func _header(text: String) -> Label:
	var l := Label.new()
	l.text = text
	l.add_theme_color_override("font_color", Color(0.75, 0.85, 1.0))
	return l


func _hsep() -> HSeparator:
	return HSeparator.new()


func _terrain_row() -> Control:
	var grid := GridContainer.new()
	grid.columns = 3
	grid.add_theme_constant_override("h_separation", 3)
	grid.add_theme_constant_override("v_separation", 3)

	# Must match the terrain texture array order in HexMetrics.GetTerrainTextures().
	var names := ["Sand", "Grass", "Mud", "Stone", "Snow", "None"]
	var group := ButtonGroup.new()
	for i in names.size():
		var idx := -1 if i == 5 else i
		var btn := Button.new()
		btn.toggle_mode = true
		btn.button_group = group
		btn.text = names[i]
		btn.custom_minimum_size = Vector2(60, 26)
		if idx >= 0 and idx < colors.size():
			btn.add_theme_color_override("font_color", colors[idx])
		if i == 0:
			btn.button_pressed = true
		btn.pressed.connect(_call_editor.bind(idx, "SetTerrainTypeIndex"))
		grid.add_child(btn)
	return grid


## A labeled slider row with an optional "apply" checkbox and live value label.
func _slider_row(parent: VBoxContainer, name: String, min_v: int, max_v: int,
		has_apply: bool, apply_method: String, value_method: String) -> void:
	var lbl := Label.new()
	lbl.text = "%s: 0" % name

	var head := HBoxContainer.new()
	head.add_theme_constant_override("separation", 4)
	if has_apply:
		var apply := CheckBox.new()
		apply.text = ""
		apply.tooltip_text = "Apply %s when painting" % name.to_lower()
		apply.button_pressed = true
		apply.toggled.connect(_call_editor.bind(apply_method))
		head.add_child(apply)
	head.add_child(lbl)
	parent.add_child(head)

	var slider := HSlider.new()
	slider.min_value = min_v
	slider.max_value = max_v
	slider.step = 1
	slider.value = 0
	slider.custom_minimum_size = Vector2(0, 16)
	slider.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	slider.value_changed.connect(func(v: float):
		lbl.text = "%s: %d" % [name, int(v)]
		_call_editor(v, value_method))
	parent.add_child(slider)


## A tri-state Ignore/Yes/No mode row.
func _mode_row(parent: VBoxContainer, name: String, method: String) -> void:
	var row := HBoxContainer.new()
	row.add_theme_constant_override("separation", 3)
	var lbl := Label.new()
	lbl.text = name
	lbl.custom_minimum_size = Vector2(42, 0)
	row.add_child(lbl)

	var group := ButtonGroup.new()
	var modes := ["—", "Yes", "No"]
	for i in modes.size():
		var b := Button.new()
		b.toggle_mode = true
		b.button_group = group
		b.text = modes[i]
		b.custom_minimum_size = Vector2(34, 24)
		if i == 0:
			b.button_pressed = true
		b.pressed.connect(_call_editor.bind(i, method))
		row.add_child(b)
	parent.add_child(row)


func _check(parent: VBoxContainer, text: String, on: bool, method: String) -> void:
	var c := CheckBox.new()
	c.text = text
	c.button_pressed = on
	c.toggled.connect(_call_editor.bind(method))
	parent.add_child(c)


func _footer_button(text: String, cb: Callable) -> Button:
	var b := Button.new()
	b.text = text
	b.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	b.pressed.connect(cb)
	return b


# --- Editor calls -----------------------------------------------------------

## Generic forwarder: bound so signals with 1 arg call editor.method(arg).
func _call_editor(value, method: String) -> void:
	if _editor != null:
		_editor.call(method, value)


func _on_new_map() -> void:
	if _new_map_menu != null:
		_new_map_menu.open_menu()


func _on_save() -> void:
	if _save_load_menu != null:
		_save_load_menu.open_menu(true)


func _on_load() -> void:
	if _save_load_menu != null:
		_save_load_menu.open_menu(false)
