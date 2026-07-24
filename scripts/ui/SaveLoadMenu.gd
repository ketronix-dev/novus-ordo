extends CanvasLayer
## Modal save/load file menu: a scrollable list of saved maps, a name field, an
## action button (Save or Load depending on mode), and a delete button.

@export var editor_path: NodePath

var _editor: Node
var _bg: Control
var _save_mode: bool = true
var _menu_label: Label
var _action_label: Button
var _name_input: LineEdit
var _list: VBoxContainer


func _ready() -> void:
	_editor = get_node_or_null(editor_path)
	layer = 2
	_build_ui()
	_bg.hide()


func _build_ui() -> void:
	_bg = ColorRect.new()
	_bg.color = Color(0, 0, 0, 0.6)
	_bg.anchor_right = 1.0
	_bg.anchor_bottom = 1.0
	_bg.mouse_filter = Control.MOUSE_FILTER_STOP
	add_child(_bg)

	var panel := PanelContainer.new()
	panel.anchor_left = 0.5
	panel.anchor_top = 0.5
	panel.anchor_right = 0.5
	panel.anchor_bottom = 0.5
	panel.offset_left = -150
	panel.offset_top = -180
	panel.offset_right = 150
	panel.offset_bottom = 180
	_bg.add_child(panel)

	var vbox := VBoxContainer.new()
	vbox.add_theme_constant_override("separation", 6)
	panel.add_child(vbox)

	_menu_label = Label.new()
	_menu_label.text = "Save Map"
	_menu_label.horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
	vbox.add_child(_menu_label)

	var scroll := ScrollContainer.new()
	scroll.custom_minimum_size = Vector2(280, 220)
	scroll.horizontal_scroll_mode = ScrollContainer.SCROLL_MODE_DISABLED
	vbox.add_child(scroll)
	_list = VBoxContainer.new()
	_list.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	scroll.add_child(_list)

	_name_input = LineEdit.new()
	_name_input.placeholder_text = "Map name"
	vbox.add_child(_name_input)

	var buttons := HBoxContainer.new()
	vbox.add_child(buttons)
	_action_label = Button.new()
	_action_label.text = "Save"
	_action_label.custom_minimum_size = Vector2(90, 28)
	_action_label.pressed.connect(_on_action)
	buttons.add_child(_action_label)
	var del := Button.new()
	del.text = "Delete"
	del.custom_minimum_size = Vector2(90, 28)
	del.pressed.connect(_on_delete)
	buttons.add_child(del)
	var cancel := Button.new()
	cancel.text = "Cancel"
	cancel.custom_minimum_size = Vector2(90, 28)
	cancel.pressed.connect(hide_menu)
	buttons.add_child(cancel)


func open_menu(save_mode: bool) -> void:
	_save_mode = save_mode
	_menu_label.text = "Save Map" if save_mode else "Load Map"
	_action_label.text = "Save" if save_mode else "Load"
	_fill_list()
	_bg.show()
	if _editor != null:
		_editor.SetCameraLocked(true)


func hide_menu() -> void:
	_bg.hide()
	if _editor != null:
		_editor.SetCameraLocked(false)


func _fill_list() -> void:
	for child in _list.get_children():
		child.queue_free()
	if _editor == null:
		return
	for map_name in _editor.ListMaps():
		var item := Button.new()
		item.text = map_name
		item.alignment = HORIZONTAL_ALIGNMENT_LEFT
		item.custom_minimum_size = Vector2(0, 22)
		item.pressed.connect(func(): _name_input.text = map_name)
		_list.add_child(item)


func _on_action() -> void:
	var map_name := _name_input.text.strip_edges()
	if map_name.is_empty() or _editor == null:
		return
	if _save_mode:
		_editor.SaveMap(map_name)
	else:
		_editor.LoadMap(map_name)
	hide_menu()


func _on_delete() -> void:
	var map_name := _name_input.text.strip_edges()
	if map_name.is_empty() or _editor == null:
		return
	_editor.DeleteMap(map_name)
	_name_input.text = ""
	_fill_list()
