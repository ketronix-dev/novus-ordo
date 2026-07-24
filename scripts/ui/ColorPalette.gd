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


func _make_label() -> Label:
	var label := Label.new()
	label.text = "Paint color"
	return label


func _on_color_selected(index: int) -> void:
	if _editor != null:
		_editor.SetPaintColor(colors[index])
