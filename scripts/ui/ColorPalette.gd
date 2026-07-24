extends PanelContainer
## Simple color-picker palette. Builds one button per color and forwards the
## selected index to the C# HexMapEditor. UI glue lives in GDScript by design.

@export var editor_path: NodePath
@export var colors: PackedColorArray = PackedColorArray([
	Color.WHITE, Color(1, 1, 0), Color(0, 1, 0), Color(0, 0.6, 1),
])

var _editor: Node


func _ready() -> void:
	_editor = get_node_or_null(editor_path)
	var vbox := VBoxContainer.new()
	add_child(vbox)
	vbox.add_child(_make_label())

	var group := ButtonGroup.new()
	for i in colors.size():
		var btn := Button.new()
		btn.toggle_mode = true
		btn.button_group = group
		btn.custom_minimum_size = Vector2(120, 28)
		btn.text = "Color %d" % (i + 1)
		btn.add_theme_color_override("font_color", colors[i])
		if i == 0:
			btn.button_pressed = true
		btn.pressed.connect(_on_color_selected.bind(i))
		vbox.add_child(btn)

	# Elevation control (simple UI -> GDScript).
	var elev_label := Label.new()
	elev_label.text = "Elevation: 0"
	vbox.add_child(elev_label)

	var elev_slider := HSlider.new()
	elev_slider.min_value = 0
	elev_slider.max_value = 6
	elev_slider.step = 1
	elev_slider.value = 0
	elev_slider.custom_minimum_size = Vector2(120, 16)
	elev_slider.value_changed.connect(_on_elevation_changed.bind(elev_label))
	vbox.add_child(elev_slider)


func _make_label() -> Label:
	var label := Label.new()
	label.text = "Paint color"
	return label


func _on_color_selected(index: int) -> void:
	if _editor != null:
		_editor.SetPaintColor(colors[index])


func _on_elevation_changed(value: float, label: Label) -> void:
	label.text = "Elevation: %d" % int(value)
	if _editor != null:
		_editor.SetElevation(value)
