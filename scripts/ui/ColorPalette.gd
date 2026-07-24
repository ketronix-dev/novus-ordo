extends PanelContainer
## Map editor UI: color palette (with a "none" option), elevation slider + toggle,
## brush size, and label visibility. UI glue lives in GDScript by design; it calls
## into the C# HexMapEditor.

@export var editor_path: NodePath
@export var new_map_menu_path: NodePath
@export var save_load_menu_path: NodePath
@export var colors: PackedColorArray = PackedColorArray([
	Color.WHITE, Color(0.9, 0.8, 0.3), Color(0.3, 0.7, 0.3), Color(0.3, 0.55, 0.9),
])

var _editor: Node
var _new_map_menu: Node
var _save_load_menu: Node


func _ready() -> void:
	_editor = get_node_or_null(editor_path)
	_new_map_menu = get_node_or_null(new_map_menu_path)
	_save_load_menu = get_node_or_null(save_load_menu_path)
	var vbox := VBoxContainer.new()
	vbox.add_theme_constant_override("separation", 4)
	add_child(vbox)

	vbox.add_child(_label("Terrain"))
	var terrain_names := ["Sand", "Grass", "Water", "Mud", "Snow"]
	var group := ButtonGroup.new()
	for i in terrain_names.size():
		var btn := Button.new()
		btn.toggle_mode = true
		btn.button_group = group
		btn.custom_minimum_size = Vector2(130, 26)
		btn.text = terrain_names[i]
		if i < colors.size():
			btn.add_theme_color_override("font_color", colors[i])
		if i == 0:
			btn.button_pressed = true
		btn.pressed.connect(_on_terrain_selected.bind(i))
		vbox.add_child(btn)

	var none_btn := Button.new()
	none_btn.toggle_mode = true
	none_btn.button_group = group
	none_btn.custom_minimum_size = Vector2(130, 26)
	none_btn.text = "--- (no terrain)"
	none_btn.pressed.connect(_on_terrain_selected.bind(-1))
	vbox.add_child(none_btn)

	# Elevation.
	var elev_toggle := CheckBox.new()
	elev_toggle.text = "Apply elevation"
	elev_toggle.button_pressed = true
	elev_toggle.toggled.connect(_on_apply_elevation)
	vbox.add_child(elev_toggle)

	var elev_label := _label("Elevation: 0")
	vbox.add_child(elev_label)
	var elev_slider := _slider(0, 6, 1, 0)
	elev_slider.value_changed.connect(_on_elevation_changed.bind(elev_label))
	vbox.add_child(elev_slider)

	# Water level.
	var water_toggle := CheckBox.new()
	water_toggle.text = "Apply water"
	water_toggle.button_pressed = true
	water_toggle.toggled.connect(_on_apply_water)
	vbox.add_child(water_toggle)

	var water_label := _label("Water: 0")
	vbox.add_child(water_label)
	var water_slider := _slider(0, 6, 1, 0)
	water_slider.value_changed.connect(_on_water_changed.bind(water_label))
	vbox.add_child(water_slider)

	# Brush size.
	var brush_label := _label("Brush: 0")
	vbox.add_child(brush_label)
	var brush_slider := _slider(0, 4, 1, 0)
	brush_slider.value_changed.connect(_on_brush_changed.bind(brush_label))
	vbox.add_child(brush_slider)

	# River mode.
	vbox.add_child(_label("River"))
	var river_row := HBoxContainer.new()
	vbox.add_child(river_row)
	var river_group := ButtonGroup.new()
	var river_modes := ["Ignore", "Yes", "No"]
	for i in river_modes.size():
		var rb := Button.new()
		rb.toggle_mode = true
		rb.button_group = river_group
		rb.text = river_modes[i]
		rb.custom_minimum_size = Vector2(42, 24)
		if i == 0:
			rb.button_pressed = true
		rb.pressed.connect(_on_river_mode.bind(i))
		river_row.add_child(rb)

	# Feature density (urban / farm / plant).
	_add_feature_control(vbox, "Urban", "SetApplyUrbanLevel", "SetUrbanLevel")
	_add_feature_control(vbox, "Farm", "SetApplyFarmLevel", "SetFarmLevel")
	_add_feature_control(vbox, "Plant", "SetApplyPlantLevel", "SetPlantLevel")
	_add_feature_control(vbox, "Special", "SetApplySpecialIndex", "SetSpecialIndex")

	# Road mode.
	vbox.add_child(_label("Road"))
	var road_row := HBoxContainer.new()
	vbox.add_child(road_row)
	var road_group := ButtonGroup.new()
	for i in river_modes.size():
		var rb := Button.new()
		rb.toggle_mode = true
		rb.button_group = road_group
		rb.text = river_modes[i]
		rb.custom_minimum_size = Vector2(42, 24)
		if i == 0:
			rb.button_pressed = true
		rb.pressed.connect(_on_road_mode.bind(i))
		road_row.add_child(rb)

	# Walled mode.
	vbox.add_child(_label("Walls"))
	var wall_row := HBoxContainer.new()
	vbox.add_child(wall_row)
	var wall_group := ButtonGroup.new()
	for i in river_modes.size():
		var wb := Button.new()
		wb.toggle_mode = true
		wb.button_group = wall_group
		wb.text = river_modes[i]
		wb.custom_minimum_size = Vector2(42, 24)
		if i == 0:
			wb.button_pressed = true
		wb.pressed.connect(_on_walled_mode.bind(i))
		wall_row.add_child(wb)

	# Toggles for Grid and Edit Mode.
	var grid_toggle := CheckBox.new()
	grid_toggle.text = "Show grid"
	grid_toggle.button_pressed = false
	grid_toggle.toggled.connect(_on_show_grid)
	vbox.add_child(grid_toggle)

	var edit_mode_toggle := CheckBox.new()
	edit_mode_toggle.text = "Edit mode"
	edit_mode_toggle.button_pressed = false
	edit_mode_toggle.toggled.connect(_on_edit_mode)
	vbox.add_child(edit_mode_toggle)

	# New / Save / Load menus.
	var new_btn := Button.new()
	new_btn.text = "New Map"
	new_btn.custom_minimum_size = Vector2(130, 26)
	new_btn.pressed.connect(_on_new_map)
	vbox.add_child(new_btn)

	var save_row := HBoxContainer.new()
	vbox.add_child(save_row)
	var save_btn := Button.new()
	save_btn.text = "Save"
	save_btn.custom_minimum_size = Vector2(63, 26)
	save_btn.pressed.connect(_on_save)
	save_row.add_child(save_btn)
	var load_btn := Button.new()
	load_btn.text = "Load"
	load_btn.custom_minimum_size = Vector2(63, 26)
	load_btn.pressed.connect(_on_load)
	save_row.add_child(load_btn)


func _add_feature_control(vbox: VBoxContainer, name: String, apply_method: String, level_method: String) -> void:
	var toggle := CheckBox.new()
	toggle.text = "Apply %s" % name.to_lower()
	toggle.button_pressed = false
	toggle.toggled.connect(_on_feature_apply.bind(apply_method))
	vbox.add_child(toggle)

	var lbl := _label("%s: 0" % name)
	vbox.add_child(lbl)
	var slider := _slider(0, 3, 1, 0)
	slider.value_changed.connect(_on_feature_level.bind(lbl, name, level_method))
	vbox.add_child(slider)


func _on_feature_apply(pressed: bool, method: String) -> void:
	if _editor != null:
		_editor.call(method, pressed)


func _on_feature_level(value: float, label: Label, name: String, method: String) -> void:
	label.text = "%s: %d" % [name, int(value)]
	if _editor != null:
		_editor.call(method, value)


func _label(text: String) -> Label:
	var l := Label.new()
	l.text = text
	return l


func _slider(min_v: float, max_v: float, step: float, value: float) -> HSlider:
	var s := HSlider.new()
	s.min_value = min_v
	s.max_value = max_v
	s.step = step
	s.value = value
	s.custom_minimum_size = Vector2(130, 16)
	return s


func _on_terrain_selected(index: int) -> void:
	if _editor != null:
		_editor.SetTerrainTypeIndex(index)


func _on_new_map() -> void:
	if _new_map_menu != null:
		_new_map_menu.open_menu()


func _on_save() -> void:
	if _save_load_menu != null:
		_save_load_menu.open_menu(true)


func _on_load() -> void:
	if _save_load_menu != null:
		_save_load_menu.open_menu(false)


func _on_apply_elevation(pressed: bool) -> void:
	if _editor != null:
		_editor.SetApplyElevation(pressed)


func _on_elevation_changed(value: float, label: Label) -> void:
	label.text = "Elevation: %d" % int(value)
	if _editor != null:
		_editor.SetElevation(value)


func _on_apply_water(pressed: bool) -> void:
	if _editor != null:
		_editor.SetApplyWaterLevel(pressed)


func _on_water_changed(value: float, label: Label) -> void:
	label.text = "Water: %d" % int(value)
	if _editor != null:
		_editor.SetWaterLevel(value)


func _on_brush_changed(value: float, label: Label) -> void:
	label.text = "Brush: %d" % int(value)
	if _editor != null:
		_editor.SetBrushSize(value)


func _on_river_mode(mode: int) -> void:
	if _editor != null:
		_editor.SetRiverMode(mode)


func _on_road_mode(mode: int) -> void:
	if _editor != null:
		_editor.SetRoadMode(mode)


func _on_walled_mode(mode: int) -> void:
	if _editor != null:
		_editor.SetWalledMode(mode)


func _on_show_grid(pressed: bool) -> void:
	if _editor != null:
		_editor.ShowGrid(pressed)


func _on_edit_mode(pressed: bool) -> void:
	if _editor != null:
		_editor.SetEditMode(pressed)
